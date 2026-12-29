using System.IO;
using System.Text.Json;
using DuckDB.NET.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.McpServer.Tools;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

public sealed class GetCandlesQuarantineTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(15, "MSFT", "BADQ");
    private readonly List<McpServerRuntime> _runtimes = new();

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private void WriteBadDailyParquet(string symbol)
        => StockAnalyzer.Core.Tests.TestHelpers.ParquetFixtureBuilder.SeedDailyOhlcvBars(
            _fixture.DailyDirectory,
            symbol,
            (new DateTime(2026, 1, 5), 100.0m, 105.0m, 95.0m, 102.0m, 1000L),
            (new DateTime(2026, 1, 6), 102.0m, 104.0m, 99.0m, -1.0m, 1000L));

    private async Task<McpMessageDispatcher> StartAsync()
    {
        var values = new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        };
        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            Path.GetTempPath());
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime.Dispatcher;
    }

    [Fact]
    public async Task QuarantinedSymbol_RemainsViewableWithWarning_WithoutSchemaChange()
    {
        WriteBadDailyParquet("BADQ");
        using (var db = new DuckDBConnectionManager())
        {
            var writableStore = new OhlcQuarantineStore(db, Options.Create(_fixture.Settings));
            await writableStore.ReconcileSymbolAsync("BADQ");
        }

        var dispatcher = await StartAsync();
        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, "sa_get_candles", """{"symbol":"BADQ","timeFrame":"D1","count":10}"""))!;

        Assert.False(McpTestSupport.IsError(response), McpTestSupport.Structured(response).ToString());
        JsonElement root = McpTestSupport.Structured(response);
        Assert.Equal(2, root.GetProperty("candles").GetArrayLength());
        string[] warnings = root.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Contains(warnings, w => w.Contains("QuarantinedInvalidOhlc", StringComparison.Ordinal) || w.Contains("NonPositivePrice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CorruptQuarantineManifest_FailsClosedWithDataUnavailable()
    {
        string qDir = Path.Combine(_fixture.Root, "Quarantine");
        Directory.CreateDirectory(qDir);
        await File.WriteAllTextAsync(Path.Combine(qDir, "ohlc_quarantine.json"), "{corrupt-json");

        var dispatcher = await StartAsync();
        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, "sa_get_candles", """{"symbol":"MSFT","timeFrame":"D1","count":10}"""))!;

        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(response));
    }

    [Fact]
    public async Task QuarantinedSymbol_StopsBacktestAndAnalyticalTools()
    {
        WriteBadDailyParquet("BADQ");
        using (var db = new DuckDBConnectionManager())
        {
            var writableStore = new OhlcQuarantineStore(db, Options.Create(_fixture.Settings));
            await writableStore.ReconcileSymbolAsync("BADQ");
        }

        var dispatcher = await StartAsync();

        const string validConditions = """{"entryLong":{"left":{"price":"Close"},"comparison":"GreaterThan","right":{"price":"Close","offset":1}},"exitLong":{"left":{"price":"Close"},"comparison":"LessThan","right":{"price":"Close","offset":1}}}""";

        using JsonDocument backtest = (await McpTestSupport.CallAsync(dispatcher, "sa_run_backtest",
            $$$"""{"symbol":"BADQ","timeFrame":"D1","allowUnregistered":true,"conditions":{{{validConditions}}}}"""))!;
        Assert.True(McpTestSupport.IsError(backtest), McpTestSupport.Structured(backtest).ToString());
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(backtest));

        using JsonDocument portfolio = (await McpTestSupport.CallAsync(dispatcher, "sa_run_portfolio_backtest",
            $$$"""{"symbols":["BADQ"],"timeFrame":"D1","allowUnregistered":true,"conditions":{{{validConditions}}}}"""))!;
        Assert.True(McpTestSupport.IsError(portfolio), McpTestSupport.Structured(portfolio).ToString());
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(portfolio));

        using JsonDocument cycles = (await McpTestSupport.CallAsync(dispatcher, "sa_analyze_cycles",
            """{"symbol":"BADQ","timeFrame":"D1","allowUnregistered":true,"lookbackBars":20}"""))!;
        Assert.True(McpTestSupport.IsError(cycles), McpTestSupport.Structured(cycles).ToString());
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(cycles));

        using JsonDocument projection = (await McpTestSupport.CallAsync(dispatcher, "sa_project_price_path",
            """{"symbol":"BADQ","timeFrame":"D1","allowUnregistered":true,"method":"Ssa"}"""))!;
        Assert.True(McpTestSupport.IsError(projection), McpTestSupport.Structured(projection).ToString());
        Assert.Equal(ToolErrorCodes.DataUnavailable, McpTestSupport.ErrorCodeOf(projection));

        var sc = new ServiceCollection();
        sc.AddStockAnalyzerReadOnlyCore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketDataSettings:DailyDataPath"] = _fixture.Settings.DailyDataPath,
            ["MarketDataSettings:WeeklyDataPath"] = _fixture.Settings.WeeklyDataPath,
            ["MarketDataSettings:MonthlyDataPath"] = _fixture.Settings.MonthlyDataPath,
            ["MarketDataSettings:MetadataPath"] = _fixture.Settings.MetadataPath,
            ["MarketDataSettings:TickerListPath"] = _fixture.Settings.TickerListPath,
        }).Build());
        using ServiceProvider sp = sc.BuildServiceProvider();
        var coreBatchLoader = new StockAnalyzer.Core.Services.Export.CoreChartBatchCandleLoader(
            sp.GetRequiredService<IReadOnlyStockAnalyzerGateway>());
        await Assert.ThrowsAsync<OhlcQuarantinedSymbolException>(() =>
            coreBatchLoader.LoadInRangeAsync("BADQ", TimeFrame.D1, null, null, 20, 20, 100, false, false, CancellationToken.None));
    }
}
