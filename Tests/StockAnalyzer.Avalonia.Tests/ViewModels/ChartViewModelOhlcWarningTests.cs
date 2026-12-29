using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class ChartViewModelOhlcWarningTests : IDisposable
{
    private readonly string _root;
    private readonly DuckDBConnectionManager _dbManager;
    private readonly IOptions<MarketDataSettings> _options;

    public ChartViewModelOhlcWarningTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_chart_ohlc_warn_" + Guid.NewGuid().ToString("N"));
        string daily = Path.Combine(_root, "Daily");
        Directory.CreateDirectory(daily);
        Directory.CreateDirectory(Path.Combine(_root, "Weekly"));
        Directory.CreateDirectory(Path.Combine(_root, "Monthly"));
        _options = Options.Create(new MarketDataSettings
        {
            DailyDataPath = daily,
            WeeklyDataPath = Path.Combine(_root, "Weekly"),
            MonthlyDataPath = Path.Combine(_root, "Monthly"),
        });
        _dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
    }

    public void Dispose()
    {
        _dbManager.Dispose();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public async Task LoadData_WithQuarantinedSymbol_DisplaysNonBlockingWarningAndDismissClearsIt()
    {
        StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvBars(
            _options.Value.DailyDataPath!,
            "BADQ",
            (new DateTime(2026, 1, 5), 100.0m, 105.0m, 95.0m, 102.0m, 1000L),
            (new DateTime(2026, 1, 6), 102.0m, 104.0m, 99.0m, -1.0m, 1000L));

        var store = new OhlcQuarantineStore(_dbManager, _options);
        await store.ReconcileSymbolAsync("BADQ");

        var dataService = new ParquetDataService(_dbManager, _options);
        var chart = new ChartViewModel(
            dataService,
            new DialogService(),
            null!,
            new MockStockAnalyzerSettings(),
            new TimeFrameManager(dataService),
            null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),
            new MockChartSettingsManager(),
            new SynchronousDispatcherService(),
            null,
            null!,
            null,
            null,
            null,
            messenger: new StrongReferenceMessenger(),
            quarantineStore: store);

        chart.Symbol = "BADQ";
        await chart.LoadDataAsync();

        Assert.Equal(2, chart.Candles.Count);
        Assert.True(chart.HasOhlcWarning);
        Assert.Contains("BADQ", chart.OhlcWarningText, StringComparison.Ordinal);

        chart.DismissOhlcWarningCommand.Execute(null);
        Assert.False(chart.HasOhlcWarning);
        Assert.Equal(string.Empty, chart.OhlcWarningText);

        // Switching to empty symbol must also keep OHLC warning cleared.
        await chart.LoadDataAsync();
        Assert.True(chart.HasOhlcWarning);
        chart.Symbol = string.Empty;
        await chart.LoadDataAsync();
        Assert.False(chart.HasOhlcWarning);
        Assert.Equal(string.Empty, chart.OhlcWarningText);
    }
}
