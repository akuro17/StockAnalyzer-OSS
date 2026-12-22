using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// Non-UI ViewModel lifecycle tests verifying that registered multi-hyphen tickers keep literal identity,
/// data loading, and persistent drawing ownership across symbol switches and RL gating.
/// </summary>
public sealed class ChartSymbolResolutionTests : IDisposable
{
    private const string MultiHyphenLiteral = "DX-Y-NYB";
    private const string MultiHyphenDotted = "DX-Y.NYB";
    private const string SyntheticFormula = "7203 - 7267";

    private readonly ChartDrawingRepository _repository;
    private readonly ChartViewModel _vm;

    public ChartSymbolResolutionTests()
    {
        var marketProvider = new StubMarketDataProvider(new[] { "AAPL", "MSFT", MultiHyphenLiteral, "7203-T", "7267-T" });
        var snapshotProvider = new DelegateSnapshotProvider(marketProvider.GetAvailableTickersAsync);
        _repository = new ChartDrawingRepository(snapshotProvider: snapshotProvider);
        var dataService = new SyntheticSymbolDataService(new MockDataService(), snapshotProvider: snapshotProvider);
        var timeFrameManager = new TimeFrameManager(dataService, maxCacheEntries: 20, snapshotProvider: snapshotProvider);
        var settingsManager = new MockChartSettingsManager();
        settingsManager.UpdatePreview(new Core.Models.Settings.GlobalChartSettings { IsSubWindowVisible = false });

        _vm = new ChartViewModel(
            dataService,
            new DialogService(),
            null!,
            new MockStockAnalyzerSettings(),
            timeFrameManager,
            null!,
            new Core.Theme.ThemeManager(),
            settingsManager,
            new SynchronousDispatcherService(),
            null,
            null!,
            marketProvider,
            null,
            null,
            new StrongReferenceMessenger(),
            _repository);
    }

    public void Dispose()
    {
        _vm.Dispose();
        string dir = PathDiscovery.ResolveDataPath(null, "Data/Drawings");
        string literalPath = Path.Combine(dir, $"{MultiHyphenLiteral}.{TimeframeType.Daily}.json");
        if (File.Exists(literalPath))
        {
            File.Delete(literalPath);
        }
    }

    [Fact]
    public async Task RegisteredMultiHyphenSymbol_PreservesLiteralSpelling_AndPersistsDrawingsAcrossSyntheticSwitch()
    {
        _vm.Symbol = MultiHyphenDotted;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_vm);

        // Must never be rewritten to "DX - Y-NYB".
        Assert.Equal(MultiHyphenLiteral, _vm.Symbol);
        Assert.True(_vm.HasData);

        var line = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 100m),
            new ChartPoint(new DateTime(2024, 1, 2), 102m));
        _vm.ObjectManager.AddObject(line);
        _vm.PersistCurrentDrawings();

        // Switch to synthetic formula: outgoing literal drawing persists; synthetic stays transient (no disk file).
        _vm.Symbol = SyntheticFormula;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_vm);
        Assert.Equal("7203-T - 7267-T", _vm.Symbol);
        Assert.Empty(_vm.ObjectManager.Objects);

        var synthLine = new HorizontalLineObject(new ChartPoint(new DateTime(2024, 1, 1), 55m));
        _vm.ObjectManager.AddObject(synthLine);
        _vm.PersistCurrentDrawings();

        string drawingsDir = PathDiscovery.ResolveDataPath(null, "Data/Drawings");
        Assert.Empty(Directory.GetFiles(drawingsDir, "*7203-T - 7267-T*"));

        // Switch back to DX-Y.NYB: persisted literal drawing is restored.
        _vm.Symbol = MultiHyphenDotted;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_vm);
        Assert.Single(_vm.ObjectManager.Objects);
        Assert.IsType<TrendLineObject>(_vm.ObjectManager.Objects[0]);
    }

    private sealed class DelegateSnapshotProvider : ISymbolLookupSnapshotProvider
    {
        private readonly Func<Task<IReadOnlyList<string>>> _getTickers;

        public DelegateSnapshotProvider(Func<Task<IReadOnlyList<string>>> getTickers)
            => _getTickers = getTickers;

        public async Task<SymbolLookupSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (SymbolLookupSnapshotScope.Current is { } scoped)
            {
                return scoped;
            }

            return new SymbolLookupSnapshot(await _getTickers().ConfigureAwait(false));
        }
    }

    private sealed class StubMarketDataProvider : IMarketDataProvider
    {
        private readonly IReadOnlyList<string> _tickers;

        public StubMarketDataProvider(IReadOnlyList<string> tickers) => _tickers = tickers;

        public Task<IReadOnlyList<string>> GetAvailableTickersAsync() => Task.FromResult(_tickers);

        public Task<IReadOnlyList<CandleData>> GetTickersDataAsync(string symbol, TimeFrame timeFrame)
            => Task.FromResult<IReadOnlyList<CandleData>>(Array.Empty<CandleData>());

        public Task<IReadOnlyList<string>> ScreenAsync(ScreeningCriteria criteria)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public ValueTask<TickerMetadata> GetMetadataAsync(string ticker)
            => ValueTask.FromResult(TickerMetadata.Unknown);

        public Task<TickerMetadata> FetchMetadataFromPythonAsync(string ticker)
            => Task.FromResult(TickerMetadata.Unknown);

        public Task<IReadOnlyDictionary<string, decimal>> GetLatestPricesAsync(IEnumerable<string> symbols)
            => Task.FromResult<IReadOnlyDictionary<string, decimal>>(new Dictionary<string, decimal>());

        public Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol)
            => Task.FromResult<DateTimeOffset?>(null);

        public Task SaveMetadataAsync(string ticker, TickerMetadata meta) => Task.CompletedTask;
        public Task AddTickerAsync(string symbol) => Task.CompletedTask;
        public Task AddTickersAsync(IEnumerable<string> symbols) => Task.CompletedTask;
        public Task RemoveTickerAsync(string symbol) => Task.CompletedTask;
        public Task RemoveTickersAsync(IEnumerable<string> symbols) => Task.CompletedTask;
        public void InvalidateMetadataCache(string ticker) { }
        public Task<int> DeleteTickerDataFromDateAsync(string symbol, DateTime cutoffDate) => Task.FromResult(0);
    }
}
